const __vite__mapDeps=(i,m=__vite__mapDeps,d=(m.f||(m.f=["assets/MapboxTerrain-ChnLijVM.js","assets/vendor-react-CpJAkXKM.js","assets/vendor-three-BjkEcI3n.js","assets/vendor-mapbox-terrain-Bg-QaeT0.js"])))=>i.map(i=>d[i]);
import{_ as le}from"./vendor-geo-CdH6HRY2.js";import{r,j as o,R as K}from"./vendor-react-CpJAkXKM.js";import{u as Z,b as ue,C as ce,T as de,G as pe,a as fe,O as me}from"./vendor-r3f-CDJVkdB8.js";import{ak as he,M as ge,i as U,n as Q,ac as _,X as $,D as J,al as ee,J as Ce,d as V,a6 as ve,a9 as xe,y as Y,Q as te,E as be,c as ye,O as we}from"./vendor-three-BjkEcI3n.js";import{P as Se,h as Ee,c as Me,d as je,b as ze,e as Pe,E as Te,a as De,S as ke,M as Le,f as Ae,T as Ne,g as He,C as Fe,t as q,k as Re,l as Ve,m as X}from"./ProjectionController-D35hPE1J.js";import{h as Ie,D as oe,d as ne,e as Oe,i as _e,s as Be}from"./index-DSE3X11k.js";const re=`
#include <clipping_planes_pars_vertex>

attribute vec3 color;
attribute float intensity;
attribute float relHeight; // NEW

varying vec3 vColor;
varying float vIntensity;
varying vec3 vNormal;
varying vec3 vModelNormal; // NEW (model space normála pre segmenter)
varying vec3 vViewPosition;
varying float vWorldZ;
varying float vRelHeight; // NEW

uniform float pointSize;

void main() {
    vColor = color;
    vIntensity = intensity;
    vRelHeight = relHeight; // NEW
    vWorldZ = position.y; // In v2, Y is altitude
    vModelNormal = length(normal) > 0.001 ? normal : vec3(0.0); // NEW
    
    // Transform normal to view space (pre headlight lighting)
    vec3 rawViewNormal = normalMatrix * normal;
    vNormal = length(rawViewNormal) > 0.001 ? normalize(rawViewNormal) : vec3(0.0);

    vec4 mvPosition = modelViewMatrix * vec4(position, 1.0);
    gl_Position = projectionMatrix * mvPosition;

    // Point size attenuation
    gl_PointSize = pointSize * (300.0 / -mvPosition.z);
    gl_PointSize = clamp(gl_PointSize, 1.0, 32.0);

    vViewPosition = - mvPosition.xyz;
    #include <clipping_planes_vertex>
}
`,ie=`
#include <clipping_planes_pars_fragment>

varying vec3 vColor;
varying float vIntensity;
varying vec3 vNormal;
varying vec3 vModelNormal; // NEW (model space normála)
varying vec3 vViewPosition;
varying float vWorldZ;
varying float vRelHeight; // NEW

uniform float brightness;
uniform float plasticity;
uniform int colorMode; // 0: original, 1: elevation, 2: natural
uniform vec3 customColor;
uniform vec3 highlightColor;
uniform float minZ;
uniform float maxZ;
uniform int uHasUsableVertexColors;
uniform int pointShape; // 0 square, 1 sphere, 2 rounded diamond, 3 hex, 4 surfel
uniform int uEnableEDL;
uniform float uEdlStrength;

// Real-time GPU segmenter uniforms
uniform int uViewMode; // 0: All, 1: Floor, 2: Ceiling, 3: Contour Floor, 4: Heatmap Floor
uniform float uHeightThreshold; // threshold for relHeight (0.0 to 1.0)
uniform float uAngleThreshold;  // threshold for normal.y (0.0 to 1.0)

float getPointShapeAlpha(vec2 coord) {
    if (pointShape == 0) {
        return 1.0;
    }

    if (pointShape == 1) {
        float circleDist = dot(coord, coord);
        return 1.0 - smoothstep(0.92, 1.0, circleDist);
    }

    if (pointShape == 2) {
        vec2 diamondCoord = vec2(
            coord.x * 0.82 + coord.y * 0.32,
            -coord.x * 0.32 + coord.y * 0.82
        );
        float diamondDist = abs(diamondCoord.x) + abs(diamondCoord.y);
        return 1.0 - smoothstep(0.92, 1.02, diamondDist);
    }

    if (pointShape == 3) {
        vec2 hexCoord = abs(coord);
        float hexDist = max(hexCoord.x * 0.8660254 + hexCoord.y * 0.5, hexCoord.y);
        return 1.0 - smoothstep(0.88, 0.98, hexDist);
    }

    if (pointShape == 4) {
        // Surfel (Continuous disk splatting with smooth border)
        float circleDist = dot(coord, coord);
        if (circleDist > 1.0) return 0.0;
        return 1.0 - smoothstep(0.75, 1.0, circleDist);
    }

    return 1.0;
}

float getPointEdgeFactor(vec2 coord) {
    if (pointShape == 0) {
        // Square border (crisp dark edge frame)
        float sq = max(abs(coord.x), abs(coord.y));
        return smoothstep(0.65, 0.94, sq);
    }
    if (pointShape == 1) {
        // Sphere/Circle border (crisp dark ring)
        float d = dot(coord, coord);
        return smoothstep(0.48, 0.92, d);
    }
    if (pointShape == 2) {
        // Diamond border
        vec2 diamondCoord = vec2(
            coord.x * 0.82 + coord.y * 0.32,
            -coord.x * 0.32 + coord.y * 0.82
        );
        float d = abs(diamondCoord.x) + abs(diamondCoord.y);
        return smoothstep(0.62, 0.93, d);
    }
    if (pointShape == 3) {
        // Hexagon border
        vec2 hexCoord = abs(coord);
        float d = max(hexCoord.x * 0.8660254 + hexCoord.y * 0.5, hexCoord.y);
        return smoothstep(0.62, 0.92, d);
    }
    if (pointShape == 4) {
        // Surfel disk edge ring
        float d = dot(coord, coord);
        return smoothstep(0.45, 0.88, d);
    }
    return 0.0;
}

vec3 getElevationColor(float z) {
    float t = clamp((z - minZ) / (maxZ - minZ), 0.0, 1.0);
    
    // Gradient stops (Blue -> Cyan -> Green -> Yellow -> Red)
    vec3 c0 = vec3(0.08, 0.18, 0.65);
    vec3 c1 = vec3(0.10, 0.48, 0.85);
    vec3 c2 = vec3(0.12, 0.78, 0.72);
    vec3 c3 = vec3(0.18, 0.87, 0.38);
    vec3 c4 = vec3(0.80, 0.94, 0.10);
    vec3 c5 = vec3(0.97, 0.60, 0.05);
    vec3 c6 = vec3(0.88, 0.10, 0.10);
    
    if (t < 0.18) return mix(c0, c1, t / 0.18);
    if (t < 0.35) return mix(c1, c2, (t - 0.18) / (0.35 - 0.18));
    if (t < 0.50) return mix(c2, c3, (t - 0.35) / (0.50 - 0.35));
    if (t < 0.65) return mix(c3, c4, (t - 0.50) / (0.65 - 0.50));
    if (t < 0.80) return mix(c4, c5, (t - 0.65) / (0.80 - 0.65));
    return mix(c5, c6, (t - 0.80) / (1.0 - 0.80));
}

void main() {
    vec2 spriteCoord = gl_PointCoord * 2.0 - 1.0;
    float shapeAlpha = getPointShapeAlpha(spriteCoord);
    if (shapeAlpha <= 0.02) discard;

    // 0. Manual Clipping with Highlight Logic
    float minClipDist = 10000.0;
    bool hasClip = false;

    #if NUM_CLIPPING_PLANES > 0
    for ( int i = 0; i < NUM_CLIPPING_PLANES; i ++ ) {
        vec4 plane = clippingPlanes[ i ];
        // Standard Three.js distance calculation in view space
        float dist = dot(vViewPosition, plane.xyz) - plane.w;
        
        if ( dist > 0.0 ) discard; // Standard clipping discard
        
        minClipDist = min(minClipDist, abs(dist));
        hasClip = true;
    }
    #endif

    // ─── Speleo Segmenter: Mold Parting Line Logic (GPU) ─────────────────────
    // Zistíme, či LiDAR model má vypočítané normály. 
    bool hasNormals = (length(vModelNormal) > 0.1);
    vec3 mNormal = hasNormals ? normalize(vModelNormal) : vec3(0.0);

    // Podlaha: body ležiace pod deliacou rovinou (uHeightThreshold)
    // Sklon nahor (mNormal.y > uAngleThreshold) odstraňuje strmé steny.
    bool isFloor = (vRelHeight < uHeightThreshold) && (!hasNormals || mNormal.y > uAngleThreshold);
    
    // Strop: body ležiace nad deliacou rovinou (uHeightThreshold)
    // Sklon nadol (mNormal.y < -uAngleThreshold) odstraňuje strmé steny.
    bool isCeiling = (vRelHeight > uHeightThreshold) && (!hasNormals || mNormal.y < -uAngleThreshold);

    if (uViewMode == 1) { // Floor only
        if (!isFloor) discard;
    } else if (uViewMode == 2) { // Ceiling only
        if (!isCeiling) discard;
    } else if (uViewMode == 3 || uViewMode == 4) { // Contour/Heatmap floor modes
        if (!isFloor) discard;
    }

    // 1. Base color selection
    vec3 baseColor;
    if (uViewMode == 4) {
        // Heatmap floor: height elevation coloring
        baseColor = getElevationColor(vWorldZ);
    } else if (uViewMode == 3) {
        // Contour floor: Draw elegant 1m contours on dark slate floor
        vec3 terrainColor = vec3(0.15, 0.20, 0.25); // Slate background
        
        float fractZ = fract(vWorldZ + 0.5) - 0.5;
        float distToContour = abs(fractZ);
        float contourWidth = 0.03; // sharp 3cm lines
        
        // Anti-aliased lines using smoothstep
        float contourIntensity = 1.0 - smoothstep(0.0, contourWidth, distToContour);
        
        // Highlight every 5th meter contour
        float isIndexContour = 1.0 - smoothstep(0.0, contourWidth * 1.5, abs(fract(vWorldZ / 5.0 + 0.5) - 0.5) * 5.0);
        
        vec3 mainContourCol = vec3(0.95, 0.75, 0.15); // Golden main contours
        vec3 subContourCol = vec3(0.65, 0.70, 0.75);  // Light silver sub-contours
        vec3 finalContourColor = mix(subContourCol, mainContourCol, isIndexContour);
        
        baseColor = mix(terrainColor, finalContourColor, contourIntensity);
    } else if (colorMode == 1) {
        baseColor = getElevationColor(vWorldZ);
    } else if (colorMode == 2) {
        baseColor = customColor; 
    } else {
        // Original mode: trust vertex colors only when the source declared real color data.
        if (uHasUsableVertexColors == 1) {
            baseColor = vColor;
        } else {
            baseColor = customColor;
        }
    }
    
    // 2. Lighting calculation (Headlight effect)
    vec3 lightDir = normalize(vec3(0.2, 0.2, 1.0));
    float dotNL = dot(vNormal, lightDir);
    float spriteShade = 1.0;
    float spriteDiffuse = 0.5;
    if (pointShape == 1) {
        float spriteDist = dot(spriteCoord, spriteCoord);
        float spriteDepth = sqrt(max(0.0, 1.0 - spriteDist));
        spriteShade = mix(0.72, 1.12, spriteDepth);
        vec3 pointSpriteNormal = normalize(vec3(spriteCoord.x * 0.45, -spriteCoord.y * 0.45, spriteDepth));
        spriteDiffuse = max(dot(pointSpriteNormal, lightDir), 0.0);
    }
    float diffuse = (length(vNormal) > 0.01) ? max(dotNL, 0.0) : spriteDiffuse;
    
    // 3. Intensity influence
    float baseIntensityEffect = 0.4 + vIntensity * 0.6;
    float brightIntensity = mix(1.0, baseIntensityEffect, plasticity);
    
    // 4. Final Shading
    float ambient = 0.4;
    float light = (ambient + (diffuse * 0.6 * plasticity)) * brightness;
    
    vec3 finalColor = baseColor * light * brightIntensity * spriteShade;
    finalColor *= mix(0.94, 1.03, shapeAlpha);
    
    // 5. Gamma correction
    finalColor = pow(finalColor, vec3(0.8 / clamp(brightness, 0.5, 2.0)));

    // 6. Point Silhouette / EDL Outline Rim (instant thin crisp black edge around disks/squares)
    float edgeFactor = getPointEdgeFactor(spriteCoord);
    if (uEnableEDL == 1) {
        float borderDarken = 0.75 * clamp(uEdlStrength, 0.5, 2.0);
        finalColor = mix(finalColor, vec3(0.01, 0.01, 0.02), edgeFactor * borderDarken);
    }

    // 7. Highlight for Clipping Edges
    if (hasClip && minClipDist < 0.15) {
        float highlightStrength = 1.0 - (minClipDist / 0.15);
        finalColor = mix(finalColor, highlightColor, highlightStrength * 0.9);
    }

    gl_FragColor = vec4(finalColor, 1.0);
}
`,We=({url:t,pointSize:e=1,brightness:d=1,plasticity:p=1,pointShape:S=oe,colorMode:T="original",customColor:m="#ffffff",highlightColor:C="#ff4444",minZ:g=-100,maxZ:P=100,clippingPlanes:h=[],viewMode:c="all",heightThreshold:D=.4,angleThreshold:N=.5,enableEDL:b=!1,edlStrength:x=1})=>{const[E,F]=r.useState(new Map),{camera:L}=Z(),H=r.useRef(null),j=r.useRef(new Map),i=r.useRef(new he),f=r.useRef(new ge),l=T==="elevation"?1:T==="natural"?2:0,v=c==="floor"?1:c==="ceiling"?2:c==="contour"?3:c==="heatmap"?4:0,y=ne(S),M=r.useMemo(()=>new U(m),[m]),R=r.useMemo(()=>new U(C),[C]);return r.useEffect(()=>{let k=!0;const s=new AbortController,I=new Worker(new URL("/dankez-caveview/v2.5.15-slx.3/assets/pointcloud.worker-CM9KUmIQ.js",import.meta.url),{type:"module"});return H.current=I,I.onmessage=z=>{const w=z.data;if(w.type==="POINTCLOUD_CHUNK"&&w.points&&w.colors&&w.normals&&w.intensity&&w.relHeight&&w.bounds&&w.id){const n=new Q;n.setAttribute("position",new _(w.points,3)),n.setAttribute("color",new _(w.colors,3)),n.setAttribute("normal",new _(w.normals,3)),n.setAttribute("intensity",new _(w.intensity,1)),n.setAttribute("relHeight",new _(w.relHeight,1)),n.computeBoundingSphere();const a=new $({uniforms:{pointSize:{value:e},brightness:{value:d},plasticity:{value:p},pointShape:{value:y},colorMode:{value:l},customColor:{value:M},highlightColor:{value:R},minZ:{value:g},maxZ:{value:P},uHasUsableVertexColors:{value:Ie(w.colors,w.vertexCount||0)?1:0},uViewMode:{value:v},uHeightThreshold:{value:D},uAngleThreshold:{value:N},uEnableEDL:{value:b?1:0},uEdlStrength:{value:x}},vertexShader:re,fragmentShader:ie,transparent:!1,depthWrite:!0,depthTest:!0,clipping:!0,clippingPlanes:h,side:J}),u=new ee(n,a);u.frustumCulled=!1;const A=new Ce(new V(w.bounds.min.x,w.bounds.min.y,w.bounds.min.z),new V(w.bounds.max.x,w.bounds.max.y,w.bounds.max.z)),O={points:u,bounds:A};j.current.set(w.id,O),F(B=>{const W=new Map(B);return W.set(w.id,O),W})}},fetch(t,{signal:s.signal}).then(z=>z.arrayBuffer()).then(z=>{k&&I.postMessage({buffer:z},[z])}).catch(z=>{z&&typeof z=="object"&&"name"in z&&z.name==="AbortError"||console.error("Failed to fetch pointcloud:",z)}),()=>{k=!1,s.abort(),I.terminate(),j.current.forEach(z=>{z.points.geometry.dispose(),Array.isArray(z.points.material)?z.points.material.forEach(w=>w.dispose()):z.points.material.dispose()}),j.current.clear(),F(new Map)}},[t]),r.useEffect(()=>{E.forEach(k=>{const s=k.points.material;s.uniforms&&(s.uniforms.pointSize&&(s.uniforms.pointSize.value=e),s.uniforms.brightness&&(s.uniforms.brightness.value=d),s.uniforms.plasticity&&(s.uniforms.plasticity.value=p),s.uniforms.pointShape&&(s.uniforms.pointShape.value=y),s.uniforms.colorMode&&(s.uniforms.colorMode.value=l),s.uniforms.customColor&&(s.uniforms.customColor.value=M),s.uniforms.highlightColor&&(s.uniforms.highlightColor.value=R),s.uniforms.minZ&&(s.uniforms.minZ.value=g),s.uniforms.maxZ&&(s.uniforms.maxZ.value=P),s.uniforms.uViewMode&&(s.uniforms.uViewMode.value=v),s.uniforms.uHeightThreshold&&(s.uniforms.uHeightThreshold.value=D),s.uniforms.uAngleThreshold&&(s.uniforms.uAngleThreshold.value=N),s.uniforms.uEnableEDL&&(s.uniforms.uEnableEDL.value=b?1:0),s.uniforms.uEdlStrength&&(s.uniforms.uEdlStrength.value=x)),s.clippingPlanes=h,s.needsUpdate=!0})},[e,d,p,y,T,m,C,M,R,g,P,h,E,c,D,N,b,x]),ue(()=>{const k=i.current,s=f.current;s.multiplyMatrices(L.projectionMatrix,L.matrixWorldInverse),k.setFromProjectionMatrix(s),E.forEach(I=>{I.points.visible=k.intersectsBox(I.bounds)})}),o.jsx("group",{children:Array.from(E.values()).map((k,s)=>o.jsx("primitive",{object:k.points},s))})};function Ue(t){const e=t.points,d=t.pointCount,p=new Float32Array(d);if(!e||d===0)return p;const T=1/Math.max(.2,Math.max(t.bounds.size.x,t.bounds.size.y,1)/280),m=new Map;for(let C=0;C<d;C++){const g=C*3,P=`${Math.floor(e[g]*T)},${Math.floor(e[g+1]*T)}`,h=e[g+2],c=m.get(P);c?(h<c.min&&(c.min=h),h>c.max&&(c.max=h)):m.set(P,{min:h,max:h})}for(let C=0;C<d;C++){const g=C*3,P=`${Math.floor(e[g]*T)},${Math.floor(e[g+1]*T)}`,h=m.get(P);if(!h){p[C]=0;continue}const c=(h.max-h.min)/2;p[C]=c>.02?(e[g+2]-(h.min+h.max)/2)/c:-1}return p}function Ze(t){const e=t.pointCount;return!t.pointColors||t.pointColors.length<e*3?!1:Oe(t,e)}function Ge(t){const e=t.pointCount;return!(!t.pointNormals||t.pointNormals.length<e*3||t.hasPointNormals===!1)}const qe=({cave:t,pointSize:e=1,brightness:d=1,plasticity:p=1,pointShape:S=oe,colorMode:T="original",customColor:m="#ffffff",highlightColor:C="#ff4444",minZ:g=-100,maxZ:P=100,clippingPlanes:h=[],viewMode:c="all",heightThreshold:D=.4,angleThreshold:N=.5,enableEDL:b=!1,edlStrength:x=1})=>{const E=T==="elevation"?1:T==="natural"?2:0,F=c==="floor"?1:c==="ceiling"?2:c==="contour"?3:c==="heatmap"?4:0,L=ne(S),H=r.useMemo(()=>new U(m),[m]),j=r.useMemo(()=>new U(C),[C]),i=r.useMemo(()=>Ze(t),[t]),f=r.useMemo(()=>{const v=t.pointCount,y=t.points;if(!y||v===0)return null;const M=new Float32Array(v*3),R=new Float32Array(v*3),k=Ge(t)?new Float32Array(v*3):null,s=new Float32Array(v),I=Ue(t),z=i&&!!t.pointColors&&t.pointColors.length>=v*3,w=!!t.pointIntensity&&t.pointIntensity.length>=v;for(let a=0;a<v;a++){const u=a*3;M[u]=y[u],M[u+1]=y[u+2],M[u+2]=-y[u+1],z?(R[u]=t.pointColors[u],R[u+1]=t.pointColors[u+1],R[u+2]=t.pointColors[u+2]):(R[u]=0,R[u+1]=0,R[u+2]=0),k&&(k[u]=t.pointNormals[u],k[u+1]=t.pointNormals[u+2],k[u+2]=-t.pointNormals[u+1]),s[a]=w?t.pointIntensity[a]:1}const n=new Q;return n.setAttribute("position",new _(M,3)),n.setAttribute("color",new _(R,3)),k&&n.setAttribute("normal",new _(k,3)),n.setAttribute("intensity",new _(s,1)),n.setAttribute("relHeight",new _(I,1)),n.computeBoundingSphere(),n},[t,t.pointNormals,i]),l=r.useMemo(()=>new $({uniforms:{pointSize:{value:e},brightness:{value:d},plasticity:{value:p},pointShape:{value:L},colorMode:{value:E},customColor:{value:H},highlightColor:{value:j},minZ:{value:g},maxZ:{value:P},uHasUsableVertexColors:{value:i?1:0},uViewMode:{value:F},uHeightThreshold:{value:D},uAngleThreshold:{value:N},uEnableEDL:{value:b?1:0},uEdlStrength:{value:x}},vertexShader:re,fragmentShader:ie,transparent:!1,depthWrite:!0,depthTest:!0,clipping:!0,clippingPlanes:h,side:J}),[]);return r.useEffect(()=>{if(f)return()=>{f.dispose()}},[f]),r.useEffect(()=>()=>{l.dispose()},[l]),r.useEffect(()=>{l.uniforms.pointSize.value=e,l.uniforms.brightness.value=d,l.uniforms.plasticity.value=p,l.uniforms.pointShape.value=L,l.uniforms.colorMode.value=E,l.uniforms.customColor.value=H,l.uniforms.highlightColor.value=j,l.uniforms.minZ.value=g,l.uniforms.maxZ.value=P,l.uniforms.uHasUsableVertexColors.value=i?1:0,l.uniforms.uViewMode.value=F,l.uniforms.uHeightThreshold.value=D,l.uniforms.uAngleThreshold.value=N,l.uniforms.uEnableEDL.value=b?1:0,l.uniforms.uEdlStrength.value=x,l.clippingPlanes=h,l.needsUpdate=!0},[l,e,d,p,L,E,H,j,g,P,i,F,D,N,h,b,x]),f?o.jsx("points",{geometry:f,material:l,frustumCulled:!1}):null},Ye=K.lazy(()=>le(()=>import("./MapboxTerrain-ChnLijVM.js"),__vite__mapDeps([0,1,2,3]))),Xe=({texture:t,color:e})=>{const{scene:d}=Z();return r.useEffect(()=>{const p=d.background;return t?d.background=t:d.background=new U(e),()=>{d.background=p,t?.dispose()}},[d,t,e]),null},Ke=({controlsRef:t,onUpdate:e})=>{const{camera:d,size:p}=Z(),S=r.useRef(new V),T=r.useRef(new te),m=r.useRef(0),C=r.useRef(-999),g=r.useRef(-1);return r.useEffect(()=>{if(!e)return;const P=()=>{const c=performance.now();if(c-m.current<60)return;const D=d.position.distanceToSquared(S.current)>1e-4,N=d.quaternion.angleTo(T.current)>.001;if(!D&&!N)return;const b=t.current?.target||new V(0,0,0),x=d.position.distanceTo(b),E=b.x-d.position.x,F=b.z-d.position.z,L=Math.round((Math.atan2(E,-F)*(180/Math.PI)+360)%360),H=x<25?0:x<60?1:x<120?2:x<300?3:x<600?4:x<1200?5:x<3e3?6:7,j=Math.abs(L-C.current)>=1,i=H!==g.current,f=d.position.distanceToSquared(S.current)>.25;if(!j&&!i&&!f&&c-m.current<150)return;m.current=c,S.current.copy(d.position),T.current.copy(d.quaternion),C.current=L,g.current=H;const l=d;e({dist:x,fov:l.fov||55,width:p.width,height:p.height,aspect:l.aspect||p.width/Math.max(p.height,1),near:l.near||.1,far:l.far||1e4,position:d.position.toArray(),quaternion:d.quaternion.toArray(),target:b.toArray()})},h=setInterval(P,100);return P(),()=>clearInterval(h)},[d,t,e,p]),null},Qe=({cave:t,trigger:e,offset:d})=>{const{camera:p,controls:S,size:T,invalidate:m}=Z();return r.useEffect(()=>{const C=t.bounds,g=d?.x||0,P=d?.z||0,h=-(d?.y||0),c=C.center.x+g,D=C.center.z+P,N=-C.center.y+h,{fitDist:b,frustumHalf:x,aspect:E}=Re(C,T,p.fov||55,"iso");p instanceof we?(p.left=-x*E,p.right=x*E,p.top=x,p.bottom=-x,p.zoom=1,p.position.set(c+b*.707,D+b*.577,N+b*.707),p.updateProjectionMatrix()):(p.position.set(c+b*.707,D+b*.577,N+b*.707),p.near=Math.max(.1,b*.001),p.far=Math.max(b*25,1e4),p.updateProjectionMatrix()),S&&S.target&&(S.target.set(c,D,N),S.update()),m()},[t,e,p,S,d,T,m]),null},$e=({isMeasuringMode:t,controlsRef:e,fitTrigger:d,cave:p,offset:S,onStationClick:T,anomalies:m,activeAnomalyId:C})=>{const{camera:g,scene:P,raycaster:h,gl:c}=Z(),D=r.useRef([]),N=r.useRef(null),b=r.useRef([]);r.useEffect(()=>()=>{b.current.forEach(i=>i.kill()),b.current=[]},[]);const x=r.useCallback(i=>{b.current=[...b.current.slice(-7),i]},[]),E=r.useCallback(i=>{const f=c.domElement.getBoundingClientRect();if(f.width===0||f.height===0)return null;const l=i.clientX-f.left,v=i.clientY-f.top;return l<0||v<0||l>f.width||v>f.height?null:new ye(l/f.width*2-1,-(v/f.height)*2+1)},[c]),F=r.useCallback((i,f)=>{e.current&&(D.current.push({pos:g.position.clone(),target:e.current.target.clone()}),D.current.length>20&&D.current.shift()),x(q(g.position,{x:i.x,y:i.y,z:i.z},{duration:1.2,ease:Ve,onUpdate:()=>{e.current&&e.current.target.lerp(f,.1)},onComplete:()=>{e.current&&(e.current.target.copy(f),e.current.update())}}))},[g,e,x]);r.useEffect(()=>{if(!C||!m||!e.current)return;const i=m.find(I=>I.id===C);if(!i)return;const f=S?.x||0,l=S?.z||0,v=-(S?.y||0),y=i.pos.x+f,M=i.pos.z+l,R=-i.pos.y+v,k=new V(y,M,R),s=new V(y+15,M+10,R+15);F(s,k)},[C,m,S,F,e]);const L=r.useCallback(()=>{const i=D.current.pop();i&&e.current&&(x(q(g.position,{x:i.pos.x,y:i.pos.y,z:i.pos.z},{duration:1,ease:X})),x(q(e.current.target,{x:i.target.x,y:i.target.y,z:i.target.z},{duration:1,ease:X,onUpdate:()=>e.current?.update()})))},[g,e,x]),H=r.useCallback(i=>{if(t)return;const f=E(i);if(!f)return;h.setFromCamera(f,g),h.params.Points={threshold:.5};const l=h.intersectObjects(P.children,!0);if(l.length>0){const v=l[0].point,y=g.position.clone(),M=new V().subVectors(v,y).normalize(),R=y.distanceTo(v),k=Math.max(0,R-3),s=y.clone().add(M.multiplyScalar(k));F(s,v)}},[g,P,h,t,F,E]),j=r.useCallback(i=>{if(N.current?.dragged||i.button!==0)return;const f=E(i);if(!f)return;h.setFromCamera(f,g),h.params.Points={threshold:.2};const v=h.intersectObjects(P.children,!0).find(y=>{let M=y.object;for(;M;){if(!M.visible)return!1;if(M.userData.measurementSource)return!0;M=M.parent}return!1});if(v){const y=v.object instanceof ee&&v.index!==void 0?new V().fromBufferAttribute(v.object.geometry.getAttribute("position"),v.index).applyMatrix4(v.object.matrixWorld):v.point;T?.(-1,i.clientX,i.clientY,i.ctrlKey||i.metaKey,Be(y,S))}},[g,P,h,t,T,E,S]);return r.useEffect(()=>{const i=y=>{N.current={x:y.clientX,y:y.clientY,dragged:!1}},f=y=>{const M=N.current;M&&Math.hypot(y.clientX-M.x,y.clientY-M.y)>5&&(M.dragged=!0)};c.domElement.addEventListener("pointerdown",i),c.domElement.addEventListener("pointermove",f),c.domElement.addEventListener("dblclick",H),c.domElement.addEventListener("click",j);const l=y=>{(y.metaKey||y.ctrlKey)&&y.key==="z"&&L()};window.addEventListener("keydown",l);const v=()=>L();return window.addEventListener("cave-navigation-undo",v),()=>{c.domElement.removeEventListener("pointerdown",i),c.domElement.removeEventListener("pointermove",f),c.domElement.removeEventListener("dblclick",H),c.domElement.removeEventListener("click",j),window.removeEventListener("keydown",l),window.removeEventListener("cave-navigation-undo",v)}},[H,j,L,c]),null},it=({cave:t,options:e,onStationClick:d,onCameraUpdate:p,onStatusChange:S,fitTrigger:T,selectedStations:m,activeProfilePoints:C,isMeasuringMode:g,manualConnection:P,anomalies:h,activeAnomalyId:c,onSurfaceOffsetChange:D,lang:N="sk"})=>{const[b,x]=r.useState(!1),[E,F]=r.useState(!0),L=r.useRef(null),H=r.useRef(null),j=r.useRef(null),i=r.useMemo(()=>{const n=t.segments?.length||0,a=t.stations?.length||0,u=t.pointCount||0,A=t.scraps?.length||0;return n>800||a>800||u>1e5||A>80},[t]),f=r.useRef(null),l=r.useRef(null);r.useEffect(()=>{if(!l.current||!L.current)return;const n=L.current,a=l.current,u=A=>{n.enabled=!A.value};return a.addEventListener("dragging-changed",u),()=>{a.removeEventListener("dragging-changed",u)}},[e.terrainCalibrationMode]);const v=r.useCallback(()=>{if(f.current&&D){const n=f.current.position;D({x:Number(n.x.toFixed(2)),y:Number((-n.z).toFixed(2)),z:Number(n.y.toFixed(2))})}},[D]),y=()=>{x(!0),F(!1),j.current&&(clearTimeout(j.current),j.current=null)},M=()=>{x(!1),j.current&&clearTimeout(j.current),j.current=setTimeout(()=>{F(!0)},180)},R=r.useCallback(()=>{b||x(!0),E&&F(!1),H.current&&clearTimeout(H.current),H.current=setTimeout(()=>{x(!1),H.current=null},400),j.current&&clearTimeout(j.current),j.current=setTimeout(()=>{F(!0)},180)},[b,E]);r.useEffect(()=>()=>{H.current&&clearTimeout(H.current),j.current&&clearTimeout(j.current)},[]);const k=Math.sqrt(t.bounds.size.x**2+t.bounds.size.y**2+t.bounds.size.z**2),s=r.useMemo(()=>{const n=t.stationLabels.filter(a=>a.gps&&a.gps.lat&&a.gps.lon);if(n.length>0){const a=n.reduce((A,O)=>A+O.gps.lat,0)/n.length,u=n.reduce((A,O)=>A+O.gps.lon,0)/n.length;return{lat:a,lng:u}}return null},[t.stationLabels]),I=r.useMemo(()=>{if(!e.colorBackground2)return null;const n=document.createElement("canvas");n.width=2,n.height=512;const a=n.getContext("2d");if(!a)return null;const u=a.createLinearGradient(0,0,0,512);u.addColorStop(0,e.colorBackground),u.addColorStop(1,e.colorBackground2),a.fillStyle=u,a.fillRect(0,0,2,512);const A=new ve(n);return A.colorSpace=xe,A},[e.colorBackground,e.colorBackground2]),z=r.useMemo(()=>{const n=[];if(e.showClipping&&n.push(new Y(new V(0,-1,0),e.clippingHeight-t.centerOffset.z)),e.showProfileClipping&&C&&C.length===2){const a=C[0],u=C[1],A=new V(a.origX-(a.centerX||0),0,-(a.origY-(a.centerY||0))),O=new V(u.origX-(a.centerX||0),0,-(u.origY-(a.centerY||0))),B=new V().subVectors(O,A).normalize();if(B.lengthSq()>1e-4){const W=new V(-B.z,0,B.x);e.profileClipFlip&&W.multiplyScalar(-1),n.push(new Y(W,-W.dot(A)-e.profileClipOffset))}}return n},[e.showClipping,e.clippingHeight,e.showProfileClipping,e.profileClipFlip,e.profileClipOffset,C,t.centerOffset.z]),w=r.useMemo(()=>e.excludeModelFromClipping?[]:z,[e.excludeModelFromClipping,z]);return o.jsxs(ce,{id:"nextgen-cave-canvas",style:{isolation:"isolate"},frameloop:e.autoRotate||b||!E?"always":"demand",dpr:i?1:typeof window<"u"&&window.devicePixelRatio>1.5?1.5:1,gl:{antialias:!i,alpha:!1,preserveDrawingBuffer:!0,powerPreference:"high-performance",localClippingEnabled:!0},camera:{fov:55,near:.1,far:Math.max(k*20,1e4)},children:[o.jsx(Xe,{texture:I,color:e.colorBackground}),o.jsx(Se,{projection:e.cameraProjection??"perspective",cave:t,controlsRef:L}),o.jsx($e,{isMeasuringMode:g,controlsRef:L,cave:t,offset:e.caveCalibrationOffset,onStationClick:d,anomalies:h,activeAnomalyId:c}),o.jsx("ambientLight",{intensity:.32}),o.jsx("hemisphereLight",{color:"#ffffff",groundColor:"#334155",intensity:.42}),o.jsx("directionalLight",{position:[4,6,3],intensity:1.15,color:"#ffffff",castShadow:!1}),o.jsx("directionalLight",{position:[-5,2,-4],intensity:.4,color:"#e2e8f0"}),o.jsx("directionalLight",{position:[-4,5,6],intensity:.6,color:"#bae6fd"}),o.jsx("directionalLight",{position:[0,-3,2],intensity:.18,color:"#fef3c7"}),(e.enableEDL??!0)&&o.jsx(Ee,{strength:e.edlStrength||1,radius:e.edlRadius||1}),o.jsxs("group",{position:[e.caveCalibrationOffset?.x||0,e.caveCalibrationOffset?.z||0,-(e.caveCalibrationOffset?.y||0)],children:[o.jsx(Me,{cave:t,options:e}),o.jsx(je,{cave:t,options:e,onStationClick:d}),o.jsx(ze,{cave:t,options:e,showSplay:e.showSplay,showAltitude:e.traverseAltitude,clippingPlanes:z,isMoving:!E,isLargeModel:i}),o.jsx("group",{visible:E,children:o.jsx(Pe,{cave:t,options:e,showNames:e.showStationNames,showAltitudes:e.showStationAlt})}),o.jsx("group",{visible:E||!i,children:o.jsx(Te,{cave:t,options:e})}),e.enableSplayWalls&&o.jsx(De,{cave:t,options:e,showAltitude:e.splayAltitude??!0,clippingPlanes:w,isMoving:!E,onStatusChange:S}),(e.showScraps||e.accurateScraps||e.scrapsWireframe)&&t.scraps?.length>0&&o.jsx(ke,{cave:t,options:e,opacity:e.scrapsOpacity,showSolid:e.showScraps&&(t.pointCount===0?e.scrapsSolid:e.smoothScraps||e.accurateScraps),showWire:e.scrapsWireframe,showAltitude:e.scrapsAltitude,smooth:e.smoothScraps&&!e.accurateScraps,showRender:e.showRenderCave,caveTexture:e.caveTexture,renderOpacity:e.renderOpacity,isMoving:b,isFullyIdle:E,clippingPlanes:z,onProcessingStart:S?n=>S({msg:n,type:"progress"}):void 0,onProcessingEnd:S?()=>S(null):void 0}),g&&o.jsx(Le,{stations:m??[]}),!g&&m&&m.length===2&&o.jsx(Ae,{p1:m[0].pos,p2:m[1].pos}),m&&m.length===3&&o.jsx(Ne,{p1:m[0].pos,p2:m[1].pos,p3:m[2].pos}),m&&m.length===1&&m[0].distToSurf!==null&&m[0].surfaceZ!==null&&o.jsx(He,{station:m[0],lang:N}),e.placedCaver&&o.jsx(Fe,{pos:e.placedCaver.pos,pose:e.placedCaver.pose,clippingPlanes:z}),o.jsxs("group",{visible:e.showScraps,userData:{measurementSource:!0},children:[t.pointCloudUrl&&o.jsx(We,{url:t.pointCloudUrl,pointSize:e.pointCloudSize||1,brightness:e.pointCloudBrightness||1,plasticity:e.pointCloudPlasticity||1,pointShape:e.pointCloudShape||"diamond",colorMode:e.pointCloudColorMode||"original",customColor:e.pointCloudCustomColor||"#b3a694",highlightColor:e.colorClippingEdges||"#ff4444",minZ:t.bounds.min.z,maxZ:t.bounds.max.z,clippingPlanes:w,viewMode:e.pointCloudViewMode||"all",heightThreshold:e.pointCloudHeightThreshold??.4,angleThreshold:e.pointCloudAngleThreshold??.5,enableEDL:e.enableEDL!==!1,edlStrength:e.edlStrength||1}),!t.pointCloudUrl&&t.points&&t.pointCount>0&&o.jsx(qe,{cave:t,pointSize:e.pointCloudSize||1,brightness:e.pointCloudBrightness||1,plasticity:e.pointCloudPlasticity||1,pointShape:e.pointCloudShape||"diamond",colorMode:e.pointCloudColorMode||"original",customColor:e.pointCloudCustomColor||"#b3a694",highlightColor:e.colorClippingEdges||"#ff4444",minZ:t.bounds.min.z,maxZ:t.bounds.max.z,clippingPlanes:w,viewMode:e.pointCloudViewMode||"all",heightThreshold:e.pointCloudHeightThreshold??.4,angleThreshold:e.pointCloudAngleThreshold??.5,enableEDL:e.enableEDL!==!1,edlStrength:e.edlStrength||1})]}),h&&h.map(n=>{const a=c===n.id,u=n.pos.x,A=n.pos.z,O=-n.pos.y;if(n.type==="chimney")return o.jsxs("group",{position:[u,A,O],children:[o.jsxs("mesh",{children:[o.jsx("coneGeometry",{args:[.4,n.size,8]}),o.jsx("meshBasicMaterial",{color:a?"#f43f5e":"#f97316",transparent:!0,opacity:a?.6:.3,wireframe:!a})]}),o.jsx("pointLight",{color:"#f97316",intensity:a?2:.5,distance:8})]},n.id);if(n.type==="window")return o.jsxs("group",{position:[u,A,O],children:[o.jsxs("mesh",{children:[o.jsx("sphereGeometry",{args:[.6,16,16]}),o.jsx("meshBasicMaterial",{color:a?"#06b6d4":"#0284c7",transparent:!0,opacity:a?.6:.3,wireframe:!a})]}),o.jsx("pointLight",{color:"#0284c7",intensity:a?2:.5,distance:6})]},n.id);if(n.type==="dome")return o.jsxs("group",{position:[u,A,O],children:[o.jsxs("mesh",{children:[o.jsx("sphereGeometry",{args:[.8,16,16]}),o.jsx("meshBasicMaterial",{color:a?"#a855f7":"#8b5cf6",transparent:!0,opacity:a?.6:.3,wireframe:!a})]}),o.jsx("pointLight",{color:"#8b5cf6",intensity:a?2:.5,distance:8})]},n.id);if(n.type==="fracture"){let B=[0,0,0];if(n.normal){const W=new V(n.normal.x,n.normal.z,-n.normal.y),se=new V(0,1,0),ae=new te().setFromUnitVectors(se,W),G=new be().setFromQuaternion(ae);B=[G.x,G.y,G.z]}return o.jsxs("group",{position:[u,A,O],children:[o.jsxs("mesh",{rotation:B,children:[o.jsx("boxGeometry",{args:[n.size,.05,n.size]}),o.jsx("meshBasicMaterial",{color:a?"#ec4899":"#d946ef",transparent:!0,opacity:a?.7:.4,wireframe:!a})]}),o.jsx("pointLight",{color:"#d946ef",intensity:a?2:.5,distance:8})]},n.id)}return null}),s&&e.showMapboxTerrain&&e.mapboxToken&&!_e()&&o.jsx("group",{ref:f,position:[e.surfaceOffset?.x||0,e.surfaceOffset?.z||0,-(e.surfaceOffset?.y||0)],children:o.jsx(K.Suspense,{fallback:null,children:o.jsx(Ye,{lat:s.lat,lng:s.lng,radius:e.mapboxRadius||2,zoom:e.mapboxZoom||13,opacity:e.mapboxOpacity||.5,visible:e.showMapboxTerrain,mapboxToken:e.mapboxToken})})}),e.terrainCalibrationMode&&e.showMapboxTerrain&&f.current&&o.jsx(de,{ref:l,object:f.current,mode:"translate",onChange:v})]}),o.jsx(Qe,{cave:t,trigger:T,offset:e.caveCalibrationOffset}),o.jsx(pe,{alignment:"bottom-right",margin:[60,60],children:o.jsx(fe,{axisColors:["#ef4444","#84cc16","#3b82f6"],labelColor:"white",labels:["V","H","J"]})}),o.jsx(me,{ref:L,makeDefault:!0,enableDamping:!i,dampingFactor:i?.2:.05,onStart:y,onEnd:M,onChange:R}),o.jsx(Ke,{controlsRef:L,onUpdate:p})]})};export{it as default};
