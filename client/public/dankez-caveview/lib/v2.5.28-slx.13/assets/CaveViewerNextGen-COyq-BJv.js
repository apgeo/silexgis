import{r,j as o}from"./vendor-react-BnPi_ygX.js";import{u as X,a as de,C as pe,T as fe,O as me}from"./vendor-r3f-DFNq7t-q.js";import{al as he,M as ge,i as Y,n as ee,ab as Z,X as te,D as oe,am as ne,J as Ce,c as W,a6 as ve,ad as xe,y as $,Q as re,E as ye,d as be,O as we}from"./vendor-three-BALlsq3a.js";import{i as Ee,k as Se,D as ie,o as se,q as Me,P as je,c as ze,t as Q,r as Pe,v as De,x as Te,h as ke,y as Le,z as J}from"./viewer-DjBTlKp8.js";import{D as Ne,i as Ae,c as He,d as Fe,b as Ve,e as Ie,E as Re,a as Be,S as We,M as Oe,g as Ue,T as Ze,h as _e,C as Ge,V as qe,j as Ye}from"./drawingPixelRatio-D8Xbf1Et.js";import"./vendor-runtime-BOO6cMhi.js";import"./vendor-geo-BJ_0MNAn.js";const ae=`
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
`,le=`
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
`,Xe=({url:t,pointSize:e=1,brightness:d=1,plasticity:p=1,pointShape:M=ie,colorMode:P="original",customColor:f="#ffffff",highlightColor:v="#ff4444",minZ:g=-100,maxZ:z=100,clippingPlanes:m=[],viewMode:l="all",heightThreshold:D=.4,angleThreshold:T=.5,enableEDL:S=!1,edlStrength:y=1})=>{const[k,I]=r.useState(new Map),{camera:R,gl:F}=X(),V=r.useRef(null),n=r.useRef(new Map),h=r.useRef(new he),i=r.useRef(new ge),c=P==="elevation"?1:P==="natural"?2:0,x=l==="floor"?1:l==="ceiling"?2:l==="contour"?3:l==="heatmap"?4:0,b=se(M),w=r.useMemo(()=>new Y(f),[f]),j=r.useMemo(()=>new Y(v),[v]);return r.useEffect(()=>{let H=!0;const a=new AbortController,O=Ee(F.domElement,"pointcloud");return V.current=O,O.onmessage=L=>{const C=L.data;if(C.type==="POINTCLOUD_CHUNK"&&C.points&&C.colors&&C.normals&&C.intensity&&C.relHeight&&C.bounds&&C.id){const B=new ee;B.setAttribute("position",new Z(C.points,3)),B.setAttribute("color",new Z(C.colors,3)),B.setAttribute("normal",new Z(C.normals,3)),B.setAttribute("intensity",new Z(C.intensity,1)),B.setAttribute("relHeight",new Z(C.relHeight,1)),B.computeBoundingSphere();const E=new te({uniforms:{pointSize:{value:e},brightness:{value:d},plasticity:{value:p},pointShape:{value:b},colorMode:{value:c},customColor:{value:w},highlightColor:{value:j},minZ:{value:g},maxZ:{value:z},uHasUsableVertexColors:{value:Se(C.colors,C.vertexCount||0)?1:0},uViewMode:{value:x},uHeightThreshold:{value:D},uAngleThreshold:{value:T},uEnableEDL:{value:S?1:0},uEdlStrength:{value:y}},vertexShader:ae,fragmentShader:le,transparent:!1,depthWrite:!0,depthTest:!0,clipping:!0,clippingPlanes:m,side:oe}),_=new ne(B,E);_.frustumCulled=!1;const s=new Ce(new W(C.bounds.min.x,C.bounds.min.y,C.bounds.min.z),new W(C.bounds.max.x,C.bounds.max.y,C.bounds.max.z)),u={points:_,bounds:s};n.current.set(C.id,u),I(A=>{const N=new Map(A);return N.set(C.id,u),N})}},fetch(t,{signal:a.signal}).then(L=>L.arrayBuffer()).then(L=>{H&&O.postMessage({buffer:L},[L])}).catch(L=>{L&&typeof L=="object"&&"name"in L&&L.name==="AbortError"||console.error("Failed to fetch pointcloud:",L)}),()=>{H=!1,a.abort(),O.terminate(),n.current.forEach(L=>{L.points.geometry.dispose(),Array.isArray(L.points.material)?L.points.material.forEach(C=>C.dispose()):L.points.material.dispose()}),n.current.clear(),I(new Map)}},[t]),r.useEffect(()=>{k.forEach(H=>{const a=H.points.material;a.uniforms&&(a.uniforms.pointSize&&(a.uniforms.pointSize.value=e),a.uniforms.brightness&&(a.uniforms.brightness.value=d),a.uniforms.plasticity&&(a.uniforms.plasticity.value=p),a.uniforms.pointShape&&(a.uniforms.pointShape.value=b),a.uniforms.colorMode&&(a.uniforms.colorMode.value=c),a.uniforms.customColor&&(a.uniforms.customColor.value=w),a.uniforms.highlightColor&&(a.uniforms.highlightColor.value=j),a.uniforms.minZ&&(a.uniforms.minZ.value=g),a.uniforms.maxZ&&(a.uniforms.maxZ.value=z),a.uniforms.uViewMode&&(a.uniforms.uViewMode.value=x),a.uniforms.uHeightThreshold&&(a.uniforms.uHeightThreshold.value=D),a.uniforms.uAngleThreshold&&(a.uniforms.uAngleThreshold.value=T),a.uniforms.uEnableEDL&&(a.uniforms.uEnableEDL.value=S?1:0),a.uniforms.uEdlStrength&&(a.uniforms.uEdlStrength.value=y)),a.clippingPlanes=m,a.needsUpdate=!0})},[e,d,p,b,P,f,v,w,j,g,z,m,k,l,D,T,S,y]),de(()=>{const H=h.current,a=i.current;a.multiplyMatrices(R.projectionMatrix,R.matrixWorldInverse),H.setFromProjectionMatrix(a),k.forEach(O=>{O.points.visible=H.intersectsBox(O.bounds)})}),o.jsx("group",{children:Array.from(k.values()).map((H,a)=>o.jsx("primitive",{object:H.points},a))})};function Ke(t){const e=t.points,d=t.pointCount,p=new Float32Array(d);if(!e||d===0)return p;const P=1/Math.max(.2,Math.max(t.bounds.size.x,t.bounds.size.y,1)/280),f=new Map;for(let v=0;v<d;v++){const g=v*3,z=`${Math.floor(e[g]*P)},${Math.floor(e[g+1]*P)}`,m=e[g+2],l=f.get(z);l?(m<l.min&&(l.min=m),m>l.max&&(l.max=m)):f.set(z,{min:m,max:m})}for(let v=0;v<d;v++){const g=v*3,z=`${Math.floor(e[g]*P)},${Math.floor(e[g+1]*P)}`,m=f.get(z);if(!m){p[v]=0;continue}const l=(m.max-m.min)/2;p[v]=l>.02?(e[g+2]-(m.min+m.max)/2)/l:-1}return p}function Qe(t){const e=t.pointCount;return!t.pointColors||t.pointColors.length<e*3?!1:Me(t,e)}function $e(t){const e=t.pointCount;return!(!t.pointNormals||t.pointNormals.length<e*3||t.hasPointNormals===!1)}const Je=({cave:t,pointSize:e=1,brightness:d=1,plasticity:p=1,pointShape:M=ie,colorMode:P="original",customColor:f="#ffffff",highlightColor:v="#ff4444",minZ:g=-100,maxZ:z=100,clippingPlanes:m=[],viewMode:l="all",heightThreshold:D=.4,angleThreshold:T=.5,enableEDL:S=!1,edlStrength:y=1})=>{const k=P==="elevation"?1:P==="natural"?2:0,I=l==="floor"?1:l==="ceiling"?2:l==="contour"?3:l==="heatmap"?4:0,R=se(M),F=r.useMemo(()=>new Y(f),[f]),V=r.useMemo(()=>new Y(v),[v]),n=r.useMemo(()=>Qe(t),[t]),h=r.useMemo(()=>{const c=t.pointCount,x=t.points;if(!x||c===0)return null;const b=new Float32Array(c*3),w=new Float32Array(c*3),j=$e(t)?new Float32Array(c*3):null,H=new Float32Array(c),a=Ke(t),O=n&&!!t.pointColors&&t.pointColors.length>=c*3,L=!!t.pointIntensity&&t.pointIntensity.length>=c;for(let B=0;B<c;B++){const E=B*3;b[E]=x[E],b[E+1]=x[E+2],b[E+2]=-x[E+1],O?(w[E]=t.pointColors[E],w[E+1]=t.pointColors[E+1],w[E+2]=t.pointColors[E+2]):(w[E]=0,w[E+1]=0,w[E+2]=0),j&&(j[E]=t.pointNormals[E],j[E+1]=t.pointNormals[E+2],j[E+2]=-t.pointNormals[E+1]),H[B]=L?t.pointIntensity[B]:1}const C=new ee;return C.setAttribute("position",new Z(b,3)),C.setAttribute("color",new Z(w,3)),j&&C.setAttribute("normal",new Z(j,3)),C.setAttribute("intensity",new Z(H,1)),C.setAttribute("relHeight",new Z(a,1)),C.computeBoundingSphere(),C},[t,t.pointNormals,n]),i=r.useMemo(()=>new te({uniforms:{pointSize:{value:e},brightness:{value:d},plasticity:{value:p},pointShape:{value:R},colorMode:{value:k},customColor:{value:F},highlightColor:{value:V},minZ:{value:g},maxZ:{value:z},uHasUsableVertexColors:{value:n?1:0},uViewMode:{value:I},uHeightThreshold:{value:D},uAngleThreshold:{value:T},uEnableEDL:{value:S?1:0},uEdlStrength:{value:y}},vertexShader:ae,fragmentShader:le,transparent:!1,depthWrite:!0,depthTest:!0,clipping:!0,clippingPlanes:m,side:oe}),[]);return r.useEffect(()=>{if(h)return()=>{h.dispose()}},[h]),r.useEffect(()=>()=>{i.dispose()},[i]),r.useEffect(()=>{i.uniforms.pointSize.value=e,i.uniforms.brightness.value=d,i.uniforms.plasticity.value=p,i.uniforms.pointShape.value=R,i.uniforms.colorMode.value=k,i.uniforms.customColor.value=F,i.uniforms.highlightColor.value=V,i.uniforms.minZ.value=g,i.uniforms.maxZ.value=z,i.uniforms.uHasUsableVertexColors.value=n?1:0,i.uniforms.uViewMode.value=I,i.uniforms.uHeightThreshold.value=D,i.uniforms.uAngleThreshold.value=T,i.uniforms.uEnableEDL.value=S?1:0,i.uniforms.uEdlStrength.value=y,i.clippingPlanes=m,i.needsUpdate=!0},[i,e,d,p,R,k,F,V,g,z,n,I,D,T,m,S,y]),h?o.jsx("points",{geometry:h,material:i,frustumCulled:!1}):null},et=null,tt=({texture:t,color:e})=>{const{scene:d}=X();return r.useEffect(()=>{const p=d.background;return t?d.background=t:d.background=new Y(e),()=>{d.background=p,t?.dispose()}},[d,t,e]),null},ot=({controlsRef:t,onUpdate:e})=>{const{camera:d,size:p}=X(),M=r.useRef(new W),P=r.useRef(new re),f=r.useRef(0),v=r.useRef(-999),g=r.useRef(-1);return r.useEffect(()=>{const z=()=>{const l=performance.now();if(l-f.current<60)return;const D=d.position.distanceToSquared(M.current)>1e-4,T=d.quaternion.angleTo(P.current)>.001;if(!D&&!T)return;const S=t.current?.target||new W(0,0,0),y=d.position.distanceTo(S),k=S.x-d.position.x,I=S.z-d.position.z,R=Math.round((Math.atan2(k,-I)*(180/Math.PI)+360)%360),F=y<25?0:y<60?1:y<120?2:y<300?3:y<600?4:y<1200?5:y<3e3?6:7,V=Math.abs(R-v.current)>=1,n=F!==g.current,h=d.position.distanceToSquared(M.current)>.25;if(!V&&!n&&!h&&l-f.current<150)return;f.current=l,M.current.copy(d.position),P.current.copy(d.quaternion),v.current=R,g.current=F;const i=d,c={dist:y,fov:i.fov||55,width:p.width,height:p.height,aspect:i.aspect||p.width/Math.max(p.height,1),near:i.near||.1,far:i.far||1e4,position:d.position.toArray(),quaternion:d.quaternion.toArray(),target:S.toArray()};e?.(c)},m=setInterval(z,100);return z(),()=>clearInterval(m)},[d,t,e,p]),null},nt=({cave:t,trigger:e,offset:d})=>{const{camera:p,controls:M,size:P,invalidate:f}=X();return r.useEffect(()=>{const v=t.bounds,g=d?.x||0,z=d?.z||0,m=-(d?.y||0),l=v.center.x+g,D=v.center.z+z,T=-v.center.y+m,{fitDist:S,frustumHalf:y,aspect:k}=ke(v,P,p.fov||55,"iso");p instanceof we?(p.left=-y*k,p.right=y*k,p.top=y,p.bottom=-y,p.zoom=1,p.position.set(l+S*.707,D+S*.577,T+S*.707),p.updateProjectionMatrix()):(p.position.set(l+S*.707,D+S*.577,T+S*.707),p.near=Math.max(.1,S*.001),p.far=Math.max(S*25,1e4),p.updateProjectionMatrix()),M&&M.target&&(M.target.set(l,D,T),M.update()),f()},[t,e,p,M,d,P,f]),null},rt=({isMeasuringMode:t,controlsRef:e,fitTrigger:d,cave:p,offset:M,onStationClick:P,anomalies:f,activeAnomalyId:v})=>{const{camera:g,scene:z,raycaster:m,gl:l}=X(),D=r.useRef([]),T=r.useRef(null),S=r.useRef([]);r.useEffect(()=>()=>{S.current.forEach(n=>n.kill()),S.current=[]},[]);const y=r.useCallback(n=>{S.current=[...S.current.slice(-7),n]},[]),k=r.useCallback(n=>{const h=l.domElement.getBoundingClientRect();if(h.width===0||h.height===0)return null;const i=n.clientX-h.left,c=n.clientY-h.top;return i<0||c<0||i>h.width||c>h.height?null:new be(i/h.width*2-1,-(c/h.height)*2+1)},[l]),I=r.useCallback((n,h)=>{e.current&&(D.current.push({pos:g.position.clone(),target:e.current.target.clone()}),D.current.length>20&&D.current.shift()),y(Q(g.position,{x:n.x,y:n.y,z:n.z},{duration:1.2,ease:Le,onUpdate:()=>{e.current&&e.current.target.lerp(h,.1)},onComplete:()=>{e.current&&(e.current.target.copy(h),e.current.update())}}))},[g,e,y]);r.useEffect(()=>{if(!v||!f||!e.current)return;const n=f.find(a=>a.id===v);if(!n)return;const h=M?.x||0,i=M?.z||0,c=-(M?.y||0),x=n.pos.x+h,b=n.pos.z+i,w=-n.pos.y+c,j=new W(x,b,w),H=new W(x+15,b+10,w+15);I(H,j)},[v,f,M,I,e]);const R=r.useCallback(()=>{const n=D.current.pop();n&&e.current&&(y(Q(g.position,{x:n.pos.x,y:n.pos.y,z:n.pos.z},{duration:1,ease:J})),y(Q(e.current.target,{x:n.target.x,y:n.target.y,z:n.target.z},{duration:1,ease:J,onUpdate:()=>e.current?.update()})))},[g,e,y]),F=r.useCallback(n=>{if(t)return;const h=k(n);if(!h)return;m.setFromCamera(h,g),m.params.Points={threshold:.5};const i=m.intersectObjects(z.children,!0);if(i.length>0){const c=i[0].point,x=g.position.clone(),b=new W().subVectors(c,x).normalize(),w=x.distanceTo(c),j=Math.max(0,w-3),H=x.clone().add(b.multiplyScalar(j));I(H,c)}},[g,z,m,t,I,k]),V=r.useCallback(n=>{if(T.current?.dragged||n.button!==0)return;const h=k(n);if(!h)return;m.setFromCamera(h,g),m.params.Points={threshold:.2};const c=m.intersectObjects(z.children,!0).find(x=>{let b=x.object;for(;b;){if(!b.visible)return!1;if(b.userData.measurementSource)return!0;b=b.parent}return!1});if(c){const x=c.object instanceof ne&&c.index!==void 0?new W().fromBufferAttribute(c.object.geometry.getAttribute("position"),c.index).applyMatrix4(c.object.matrixWorld):c.point;P?.(-1,n.clientX,n.clientY,n.ctrlKey||n.metaKey,Pe(x,M))}},[g,z,m,t,P,k,M]);return r.useEffect(()=>{const n=w=>{T.current={x:w.clientX,y:w.clientY,dragged:!1}},h=w=>{const j=T.current;j&&Math.hypot(w.clientX-j.x,w.clientY-j.y)>5&&(j.dragged=!0)};l.domElement.addEventListener("pointerdown",n),l.domElement.addEventListener("pointermove",h),l.domElement.addEventListener("dblclick",F),l.domElement.addEventListener("click",V);const i=w=>{const j=w;(j.metaKey||j.ctrlKey)&&j.key==="z"&&R()},c=De(l.domElement),x=Te(l.domElement);c.addEventListener("keydown",i);const b=()=>R();return x.addEventListener("cave-navigation-undo",b),()=>{l.domElement.removeEventListener("pointerdown",n),l.domElement.removeEventListener("pointermove",h),l.domElement.removeEventListener("dblclick",F),l.domElement.removeEventListener("click",V),c.removeEventListener("keydown",i),x.removeEventListener("cave-navigation-undo",b)}},[F,V,R,l]),null},pt=({cave:t,options:e,onStationClick:d,cameraStore:p,onStatusChange:M,fitTrigger:P,selectedStations:f,activeProfilePoints:v,isMeasuringMode:g,manualConnection:z,anomalies:m,activeAnomalyId:l,onSurfaceOffsetChange:D,lang:T="sk",preserveDrawingBuffer:S=!1,onContextLost:y,cameraLink:k,pixelRatioCap:I=1.5,powerPreference:R="high-performance"})=>{const[F,V]=r.useState(!1),[n,h]=r.useState(!0),i=r.useRef(null),c=r.useRef(null),x=r.useRef(null),b=r.useMemo(()=>{const s=t.segments?.length||0,u=t.stations?.length||0,A=t.pointCount||0,N=t.scrapCount||t.scraps?.length||0;return s>800||u>800||A>1e5||N>80},[t]),w=r.useRef(null),j=r.useRef(null);r.useEffect(()=>{if(!j.current||!i.current)return;const s=i.current,u=j.current,A=N=>{s.enabled=!N.value};return u.addEventListener("dragging-changed",A),()=>{u.removeEventListener("dragging-changed",A)}},[e.terrainCalibrationMode]);const H=r.useCallback(()=>{if(w.current&&D){const s=w.current.position;D({x:Number(s.x.toFixed(2)),y:Number((-s.z).toFixed(2)),z:Number(s.y.toFixed(2))})}},[D]),a=()=>{V(!0),h(!1),x.current&&(clearTimeout(x.current),x.current=null)},O=()=>{V(!1),x.current&&clearTimeout(x.current),x.current=setTimeout(()=>{h(!0)},180)},L=r.useCallback(()=>{F||V(!0),n&&h(!1),c.current&&clearTimeout(c.current),c.current=setTimeout(()=>{V(!1),c.current=null},400),x.current&&clearTimeout(x.current),x.current=setTimeout(()=>{h(!0)},180)},[F,n]);r.useEffect(()=>()=>{c.current&&clearTimeout(c.current),x.current&&clearTimeout(x.current)},[]);const C=Math.sqrt(t.bounds.size.x**2+t.bounds.size.y**2+t.bounds.size.z**2);r.useMemo(()=>{const s=t.stationLabels.filter(u=>u.gps&&u.gps.lat&&u.gps.lon);if(s.length>0){const u=s.reduce((N,U)=>N+U.gps.lat,0)/s.length,A=s.reduce((N,U)=>N+U.gps.lon,0)/s.length;return{lat:u,lng:A}}return null},[t.stationLabels]);const B=r.useMemo(()=>{if(!e.colorBackground2)return null;const s=document.createElement("canvas");s.width=2,s.height=512;const u=s.getContext("2d");if(!u)return null;const A=u.createLinearGradient(0,0,0,512);A.addColorStop(0,e.colorBackground),A.addColorStop(1,e.colorBackground2),u.fillStyle=A,u.fillRect(0,0,2,512);const N=new ve(s);return N.colorSpace=xe,N},[e.colorBackground,e.colorBackground2]),E=r.useMemo(()=>{const s=[];if(e.showClipping&&s.push(new $(new W(0,-1,0),e.clippingHeight-t.centerOffset.z)),e.showProfileClipping&&v&&v.length===2){const u=v[0],A=v[1],N=new W(u.origX-(u.centerX||0),0,-(u.origY-(u.centerY||0))),U=new W(A.origX-(u.centerX||0),0,-(A.origY-(u.centerY||0))),G=new W().subVectors(U,N).normalize();if(G.lengthSq()>1e-4){const q=new W(-G.z,0,G.x);e.profileClipFlip&&q.multiplyScalar(-1),s.push(new $(q,-q.dot(N)-e.profileClipOffset))}}return s},[e.showClipping,e.clippingHeight,e.showProfileClipping,e.profileClipFlip,e.profileClipOffset,v,t.centerOffset.z]),_=r.useMemo(()=>e.excludeModelFromClipping?[]:E,[e.excludeModelFromClipping,E]);return o.jsxs(pe,{id:"nextgen-cave-canvas",style:{isolation:"isolate"},resize:{scroll:!1},frameloop:e.autoRotate||F||!n?"always":"demand",dpr:Ye(typeof window<"u"?window.devicePixelRatio:1,I,b),gl:{antialias:!b,alpha:!1,preserveDrawingBuffer:S,powerPreference:R,localClippingEnabled:!0},camera:{fov:55,near:.1,far:Math.max(C*20,1e4)},children:[o.jsx(Ne,{onContextLost:y}),o.jsx(tt,{texture:B,color:e.colorBackground}),o.jsx(je,{projection:e.cameraProjection??"perspective",cave:t,controlsRef:i}),o.jsx(rt,{isMeasuringMode:g,controlsRef:i,cave:t,offset:e.caveCalibrationOffset,onStationClick:d,anomalies:m,activeAnomalyId:l}),o.jsx("ambientLight",{intensity:.32}),o.jsx("hemisphereLight",{color:"#ffffff",groundColor:"#334155",intensity:.42}),o.jsx("directionalLight",{position:[4,6,3],intensity:1.15,color:"#ffffff",castShadow:!1}),o.jsx("directionalLight",{position:[-5,2,-4],intensity:.4,color:"#e2e8f0"}),o.jsx("directionalLight",{position:[-4,5,6],intensity:.6,color:"#bae6fd"}),o.jsx("directionalLight",{position:[0,-3,2],intensity:.18,color:"#fef3c7"}),(e.enableEDL??!0)&&o.jsx(Ae,{strength:e.edlStrength||1,radius:e.edlRadius||1}),o.jsxs("group",{position:[e.caveCalibrationOffset?.x||0,e.caveCalibrationOffset?.z||0,-(e.caveCalibrationOffset?.y||0)],children:[o.jsx(He,{cave:t,options:e}),o.jsx(Fe,{cave:t,options:e,onStationClick:d}),o.jsx(Ve,{cave:t,options:e,showSplay:e.showSplay,clippingPlanes:E,isMoving:!n,isLargeModel:b}),o.jsx("group",{visible:n,children:o.jsx(Ie,{cave:t,options:e,showNames:e.showStationNames,showAltitudes:e.showStationAlt})}),o.jsx("group",{visible:n||!b,children:o.jsx(Re,{cave:t,options:e})}),e.enableSplayWalls&&o.jsx(Be,{lang:T,cave:t,options:e,showAltitude:e.splayAltitude??!0,clippingPlanes:_,isMoving:!n,onStatusChange:M}),(e.showScraps||e.accurateScraps||e.scrapsWireframe)&&((t.scraps?.length??0)>0||(t.prebuiltScrapBuffers?.vertexCount??0)>0)&&o.jsx(We,{lang:T,cave:t,options:e,opacity:e.scrapsOpacity,showSolid:e.showScraps&&(t.pointCount===0?e.scrapsSolid:e.smoothScraps||e.accurateScraps),showWire:e.scrapsWireframe,showAltitude:e.scrapsAltitude,smooth:e.smoothScraps&&!e.accurateScraps,showRender:e.showRenderCave,caveTexture:e.caveTexture,renderOpacity:e.renderOpacity,isMoving:F,isFullyIdle:n,clippingPlanes:E,onProcessingStart:M?s=>M({msg:s,type:"progress"}):void 0,onProcessingEnd:M?()=>M(null):void 0}),g&&o.jsx(Oe,{stations:f??[]}),!g&&f&&f.length===2&&o.jsx(Ue,{p1:f[0].pos,p2:f[1].pos}),f&&f.length===3&&o.jsx(Ze,{p1:f[0].pos,p2:f[1].pos,p3:f[2].pos}),f&&f.length===1&&f[0].distToSurf!==null&&f[0].surfaceZ!==null&&o.jsx(_e,{station:f[0],lang:T}),e.placedCaver&&o.jsx(Ge,{pos:e.placedCaver.pos,pose:e.placedCaver.pose,clippingPlanes:E}),o.jsxs("group",{visible:e.showScraps,userData:{measurementSource:!0},children:[t.pointCloudUrl&&o.jsx(Xe,{url:t.pointCloudUrl,pointSize:e.pointCloudSize||1,brightness:e.pointCloudBrightness||1,plasticity:e.pointCloudPlasticity||1,pointShape:e.pointCloudShape||"diamond",colorMode:e.pointCloudColorMode||"original",customColor:e.pointCloudCustomColor||"#b3a694",highlightColor:e.colorClippingEdges||"#ff4444",minZ:t.bounds.min.z,maxZ:t.bounds.max.z,clippingPlanes:_,viewMode:e.pointCloudViewMode||"all",heightThreshold:e.pointCloudHeightThreshold??.4,angleThreshold:e.pointCloudAngleThreshold??.5,enableEDL:e.enableEDL!==!1,edlStrength:e.edlStrength||1}),!t.pointCloudUrl&&t.points&&t.pointCount>0&&o.jsx(Je,{cave:t,pointSize:e.pointCloudSize||1,brightness:e.pointCloudBrightness||1,plasticity:e.pointCloudPlasticity||1,pointShape:e.pointCloudShape||"diamond",colorMode:e.pointCloudColorMode||"original",customColor:e.pointCloudCustomColor||"#b3a694",highlightColor:e.colorClippingEdges||"#ff4444",minZ:t.bounds.min.z,maxZ:t.bounds.max.z,clippingPlanes:_,viewMode:e.pointCloudViewMode||"all",heightThreshold:e.pointCloudHeightThreshold??.4,angleThreshold:e.pointCloudAngleThreshold??.5,enableEDL:e.enableEDL!==!1,edlStrength:e.edlStrength||1})]}),m&&m.map(s=>{const u=l===s.id,A=s.pos.x,N=s.pos.z,U=-s.pos.y;if(s.type==="chimney")return o.jsxs("group",{position:[A,N,U],children:[o.jsxs("mesh",{children:[o.jsx("coneGeometry",{args:[.4,s.size,8]}),o.jsx("meshBasicMaterial",{color:u?"#f43f5e":"#f97316",transparent:!0,opacity:u?.6:.3,wireframe:!u})]}),o.jsx("pointLight",{color:"#f97316",intensity:u?2:.5,distance:8})]},s.id);if(s.type==="window")return o.jsxs("group",{position:[A,N,U],children:[o.jsxs("mesh",{children:[o.jsx("sphereGeometry",{args:[.6,16,16]}),o.jsx("meshBasicMaterial",{color:u?"#06b6d4":"#0284c7",transparent:!0,opacity:u?.6:.3,wireframe:!u})]}),o.jsx("pointLight",{color:"#0284c7",intensity:u?2:.5,distance:6})]},s.id);if(s.type==="dome")return o.jsxs("group",{position:[A,N,U],children:[o.jsxs("mesh",{children:[o.jsx("sphereGeometry",{args:[.8,16,16]}),o.jsx("meshBasicMaterial",{color:u?"#a855f7":"#8b5cf6",transparent:!0,opacity:u?.6:.3,wireframe:!u})]}),o.jsx("pointLight",{color:"#8b5cf6",intensity:u?2:.5,distance:8})]},s.id);if(s.type==="fracture"){let G=[0,0,0];if(s.normal){const q=new W(s.normal.x,s.normal.z,-s.normal.y),ue=new W(0,1,0),ce=new re().setFromUnitVectors(ue,q),K=new ye().setFromQuaternion(ce);G=[K.x,K.y,K.z]}return o.jsxs("group",{position:[A,N,U],children:[o.jsxs("mesh",{rotation:G,children:[o.jsx("boxGeometry",{args:[s.size,.05,s.size]}),o.jsx("meshBasicMaterial",{color:u?"#ec4899":"#d946ef",transparent:!0,opacity:u?.7:.4,wireframe:!u})]}),o.jsx("pointLight",{color:"#d946ef",intensity:u?2:.5,distance:8})]},s.id)}return null}),et,e.terrainCalibrationMode&&e.showMapboxTerrain&&w.current&&o.jsx(fe,{ref:j,object:w.current,mode:"translate",onChange:H})]}),o.jsx(nt,{cave:t,trigger:P,offset:e.caveCalibrationOffset}),o.jsx(qe,{visible:e.showHud!==!1,lang:T}),k&&o.jsx(ze,{cave:t,link:k}),o.jsx(me,{ref:i,makeDefault:!0,enableDamping:!b,dampingFactor:b?.2:.05,onStart:a,onEnd:O,onChange:L}),o.jsx(ot,{controlsRef:i,onUpdate:p.publish})]})};export{pt as default};
